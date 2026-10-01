# Mock target definitions: no live WS Pro writes.
#
# Mock test suite for valve curves that already exist in the target network (for
# example WS Pro defaults). An identical curve is reused, a differing one is a
# conflict, and original curves must survive failures and rollbacks unchanged.
# Reuses the fakes from structured_import_checks.rb; run under Exchange Ruby.
require_relative 'structured_import_checks'
# Existing-curve checks.
module CCTechCurveChecks
  def self.run
    check=lambda { |ok,label| raise label unless ok; puts "PASS: #{label}" }
    f=lambda { |name,type,children=nil| CCTechStructureChecks::Field.new(name,type,children,false) }
    # Schema: nodes, an empty pipe table and a valve curve table with points.
    defs={'wn_node'=>[f.call('node_id','String'),f.call('x','Double'),f.call('y','Double'),f.call('z','Double')],
      'wn_pipe'=>[], 'wn_valve_curve'=>[f.call('curve_id','String'),f.call('user_defined','Boolean'),f.call('power','Double'),f.call('curve','WSStructure',[f.call('x','Double'),f.call('y','Double')])]}
    # Plan: one node plus a built-in (non user-defined) 'GATE' curve with no points.
    source='curve fixture'
    base={'mappingVersion'=>'wspro-structured-v3','state'=>'PreflightPassed','blockers'=>[],
      'unitsPolicy'=>'Native units and CRS explicitly confirmed for this source and target','sourceSha256'=>Digest::SHA256.hexdigest(source).upcase,
      'rows'=>[{'table'=>'wn_node','values'=>{'node_id'=>'N1','x'=>0,'y'=>1,'z'=>2}},
      {'table'=>'wn_valve_curve','values'=>{'curve_id'=>'GATE','user_defined'=>'false','power'=>'1.0','curve'=>{'kind'=>'structure','rows'=>[]}}}]}
    # Builds a target already holding the GATE curve, with a rollback that restores
    # the data saved at transaction_begin (like real WS Pro).
    make=lambda do
      app=CCTechStructureChecks::App.new(defs); net=app.current_network
      row=net.new_row_object('wn_valve_curve');row['curve_id']='GATE';row['user_defined']=false;row['power']=1.0;row.write
      net.define_singleton_method(:transaction_begin) { @begins+=1; @saved=@data.transform_values { |rs| rs.dup } }
      net.define_singleton_method(:transaction_rollback) { @rollbacks+=1; @data=@saved.transform_values { |rs| rs.dup } }
      app
    end
    # Identical existing curve is reused; only the node is created.
    app=make.call; expected=CCTechTargetInspection.identity(app)
    result=CCTechTypedImport.run(JSON.generate(base),source,app,expected,lambda{|*a|true},lambda{false})
    check.call(result['state']=='Committed' && result['created']=={'wn_node'=>1} && result['reused']=={'wn_valve_curve'=>1} && result['verified']['wn_valve_curve']==1,'Identical default reused; counts distinguish created and verified')
    # Same curve ID with a different scalar value is a conflict.
    app=make.call;app.current_network.data['wn_valve_curve'].first['power']=2.0
    begin;CCTechTypedImport.validate_plan!(base,source,app,expected);raise 'Conflict accepted';rescue RuntimeError=>e;check.call(e.message.include?('Curve conflict:') && e.message.include?('power'),'Same-ID different scalar content blocks');end
    # Same curve ID with different curve points is a conflict.
    app=make.call;app.current_network.data['wn_valve_curve'].first['curve'].rows << {'x'=>0.0,'y'=>1.0}
    begin;CCTechTypedImport.validate_plan!(base,source,app,expected);raise 'Points accepted';rescue RuntimeError=>e;check.call(e.message.include?('Curve conflict:'),'Different structured points block');end
    # A failed write leaves the original curve untouched.
    app=make.call;app.current_network.fault='second-write'
    result=CCTechTypedImport.run(JSON.generate(base),source,app,expected,lambda{|*a|true},lambda{false})
    check.call(result['state']=='RolledBack' && app.current_network.data['wn_node'].empty? && app.current_network.data['wn_valve_curve'].first['power']==1.0,'Failed write preserves original curve baseline')
    # A rollback that damages the original curve is detected before commit.
    app=make.call;app.current_network.define_singleton_method(:transaction_rollback) { @data['wn_node'].clear; @data['wn_valve_curve'].first['power']=99.0 }
    result=CCTechTypedImport.run(JSON.generate(base),source,app,expected,lambda{|*a|true},lambda{false})
    check.call(result['state']=='OutcomeUnknown' && app.current_network.commits==0,'Damaged rollback baseline cannot reach commit')
    # A new user-defined curve is created alongside the existing one.
    app=make.call;missing=Marshal.load(Marshal.dump(base));missing['rows'][1]['values']['curve_id']='CUSTOM';missing['rows'][1]['values']['user_defined']='true';missing['rows'][1]['values']['curve']['rows']=[{'x'=>0,'y'=>1}]
    result=CCTechTypedImport.run(JSON.generate(missing),source,app,expected,lambda{|*a|true},lambda{false})
    check.call(result['state']=='Committed' && app.current_network.data['wn_valve_curve'].length==2 && result['created']['wn_valve_curve']==1,'Missing curve created and unrelated original curve retained')
    # Same failure scenario with a transfer node instead of a normal node.
    defs['wn_transfer_node']=defs['wn_node']
    transfer=Marshal.load(Marshal.dump(base));transfer['rows'][0]['table']='wn_transfer_node'
    app=make.call;app.current_network.fault='second-write'
    result=CCTechTypedImport.run(JSON.generate(transfer),source,app,expected,lambda{|*a|true},lambda{false})
    check.call(result['state']=='RolledBack' && app.current_network.data['wn_transfer_node'].empty? && app.current_network.data['wn_valve_curve'].first['power']==1.0,'Transfer-node failure preserves original target curves')
    puts '7 curve checks passed (mock only).'
  end
end
# Run the checks when this file is loaded.
CCTechCurveChecks.run
