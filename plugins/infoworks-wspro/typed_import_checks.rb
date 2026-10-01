# Safe mock-only checks: may be run with embedded Ruby, never calls WSApplication.
#
# Mock test suite for typed_import.rb, run under WS Pro's Exchange Ruby. Fake
# network/app objects stand in for WS Pro; no real WS Pro data is read or changed.
# Covers the happy path, injected write/read-back/commit/rollback faults,
# cancellation, claim refusal, source tampering, invalid values, transfer nodes,
# dependency order and GC pausing. Other *_checks.rb files reuse these mocks.
# Prints PASS lines; raises on the first failed check.
require 'json'
require 'digest'
require_relative 'typed_import'
# Mock WS Pro objects plus the check runner.
module CCTechImportChecks
  # Minimal stand-ins for WS Pro field, table, model and database objects.
  Field = Struct.new(:name,:data_type)
  Table = Struct.new(:fields)
  Model = Struct.new(:id,:type)
  Database = Struct.new(:guid)
  # Fake row object. Writes append to the network data. Fault 'readback' returns a
  # wrong x value on read; 'write' and 'second-write' make row.write fail.
  class Row
    def initialize(net,table); @net=net; @table=table; @values={}; end
    def []=(key,value); @values[key]=value; end
    def [](key); value=@values[key]; @net.fault=='readback' && key=='x' ? value+1 : value; end
    def write
      raise 'Injected write failure' if @net.fault=='write' || (@net.fault=='second-write' && @net.begins==2)
      @net.data[@table] << self
    end
  end
  # Fake network with a small node/pipe schema, transaction counters and injectable
  # faults: 'commit' (commit raises), 'post-commit' (data changes after commit),
  # 'rollback' (rollback raises). Rollback simply clears all tables.
  class Network
    attr_accessor :fault,:begins,:commits,:rollbacks
    attr_reader :data,:schema
    def initialize(fault)
      @schema={'wn_node'=>{'node_id'=>'String','x'=>'Double','y'=>'Double','z'=>'Double'},'wn_pipe'=>{'us_node_id'=>'String','ds_node_id'=>'String','link_suffix'=>'String','length'=>'Double','diameter'=>'Double'}}
      @fault=fault; @data={'wn_node'=>[],'wn_pipe'=>[]}; @begins=0;@commits=0;@rollbacks=0
    end
    def model_object; Model.new(1,'Model Network'); end
    def table_names; @data.keys; end
    def row_objects(table); @data.fetch(table); end
    def table(name); Table.new(@schema.fetch(name).map { |k,v| Field.new(k,v) }); end
    def new_row_object(table); Row.new(self,table); end
    def transaction_begin; @begins+=1; end
    def transaction_commit; @commits+=1; raise 'Lost commit reply' if @fault=='commit'; @data['wn_node'].first['x']=999 if @fault=='post-commit'; end
    def transaction_rollback
      @rollbacks+=1;raise 'Rollback failure' if @fault=='rollback'
      @data.each_value(&:clear)
    end
  end
  # Fake WSApplication exposing the current network and database GUID.
  class App
    attr_reader :current_network
    def initialize(fault); @current_network=Network.new(fault); end
    def current_database; Database.new('11111111-1111-1111-1111-111111111111'); end
  end
  # Runs every scenario; each check raises with its name if the condition fails.
  def self.run
    checks=0
    check=lambda { |ok,name| raise name unless ok; puts "PASS: #{name}"; checks+=1 }
    # A valid plan with two nodes and one pipe, matching the mock source bytes.
    source='mock source'
    plan={'mappingVersion'=>'wspro-structured-v3','state'=>'PreflightPassed','blockers'=>[],
      'unitsPolicy'=>'Native units and CRS explicitly confirmed for this source and target','sourceSha256'=>Digest::SHA256.hexdigest(source).upcase,
      'rows'=>[
        {'table'=>'wn_node','values'=>{'node_id'=>'N1','x'=>0.0,'y'=>1.0,'z'=>2.0}},
        {'table'=>'wn_node','values'=>{'node_id'=>'N2','x'=>3.0,'y'=>4.0,'z'=>5.0}},
        {'table'=>'wn_pipe','values'=>{'us_node_id'=>'N1','ds_node_id'=>'N2','link_suffix'=>'1','length'=>10.0,'diameter'=>100.0}}
      ]}
    # Happy path: qualification rollback then one commit, all three rows verified.
    app=App.new('')
    expected=CCTechTargetInspection.identity(app)
    result=CCTechTypedImport.run(JSON.generate(plan),source,app,expected,lambda { |*args| true },lambda {false})
    check.call(result['state']=='Committed' && result['rows']==3 && app.current_network.commits==1,'Mock commit verifies three rows')
    # Faults inside the transaction must roll back and leave the target empty.
    ['write','readback','second-write'].each do |fault|
      app=App.new(fault)
      result=CCTechTypedImport.run(JSON.generate(plan),source,app,expected,lambda { |*args| true },lambda {false})
      check.call(result['state']=='RolledBack' && app.current_network.data.values.all?(&:empty?) && app.current_network.commits==0,"#{fault} restores empty target")
    end
    # Data differing after commit: must report OutcomeUnknown, never success.
    app=App.new('post-commit')
    result=CCTechTypedImport.run(JSON.generate(plan),source,app,expected,lambda { |*args| true },lambda {false})
    check.call(result['state']=='OutcomeUnknown' && app.current_network.commits==1 && app.current_network.rollbacks==1,'Post-commit mismatch never claims success or retries')
    # Commit raising: the commit may have happened, so the outcome is unknown.
    app=App.new('commit')
    result=CCTechTypedImport.run(JSON.generate(plan),source,app,expected,lambda { |*args| true },lambda {false})
    check.call(result['state']=='OutcomeUnknown' && app.current_network.rollbacks==1,'Uncertain commit is never described as rolled back')
    # Rollback raising (triggered by a late cancellation): outcome is unknown.
    app=App.new('rollback');ticks=0
    result=CCTechTypedImport.run(JSON.generate(plan),source,app,expected,lambda { |*args| true },lambda {ticks+=1; ticks>3})
    check.call(result['state']=='OutcomeUnknown','Rollback failure remains uncertain')
    # Cancellation before commit rolls back cleanly.
    app=App.new('');ticks=0
    result=CCTechTypedImport.run(JSON.generate(plan),source,app,expected,lambda { |*args| true },lambda {ticks+=1;ticks>3})
    check.call(result['state']=='RolledBack' && app.current_network.commits==0,'Cancellation before commit rolls back')
    # A refused durable claim must stop before any transaction begins.
    app=App.new('')
    begin
      CCTechTypedImport.run(JSON.generate(plan),source,app,expected,lambda { |*args| false },lambda {false})
      raise 'Denied claim executed'
    rescue StandardError => e
      check.call(e.message=='Durable import claim refused' && app.current_network.begins==0,'Denied claim never starts a transaction')
    end
    # Source bytes that do not match the plan checksum are refused before writes.
    app=App.new('')
    begin
      CCTechTypedImport.run(JSON.generate(plan),'tampered',app,expected,lambda { |*args| true },lambda {false})
      raise 'Hash mismatch executed'
    rescue StandardError => e
      check.call(e.message=='Source checksum changed' && app.current_network.begins==0,'Changed source never starts a transaction')
    end
    # An invalid numeric value is caught by validation before claim or write.
    app=App.new(''); original=Marshal.load(Marshal.dump(plan));original['rows'][0]['values']['x']='invalid'
    begin
      CCTechTypedImport.run(JSON.generate(original),source,app,expected,lambda { |*args| true },lambda {false})
      raise 'Invalid value executed'
    rescue StandardError => e
      check.call(e.message.include?('Invalid numeric syntax') && app.current_network.begins==0,'Invalid field type blocks before claim/write')
    end
    # A rollback that silently does nothing is detected and never reaches commit.
    app=App.new('');app.current_network.define_singleton_method(:transaction_rollback) { }
    result=CCTechTypedImport.run(JSON.generate(plan),source,app,expected,lambda { |*args| true },lambda {false})
    check.call(result['state']=='OutcomeUnknown' && app.current_network.commits==0,'No-op rollback cannot reach commit')
    # A network without transaction_rollback is refused before any change.
    app=App.new('');app.current_network.singleton_class.send(:undef_method,:transaction_rollback)
    begin
      CCTechTypedImport.run(JSON.generate(plan),source,app,expected,lambda { |*args| true },lambda {false})
      raise 'Missing rollback executed'
    rescue StandardError => e
      check.call(e.message.include?('transaction method unavailable') && app.current_network.begins==0,'Missing rollback method blocks before mutation')
    end
    # Transfer-node scenarios: a wn_transfer_node with a flag field replaces node N1.
    transfer_plan=Marshal.load(Marshal.dump(plan))
    transfer_plan['rows'][0]['table']='wn_transfer_node'
    transfer_plan['rows'][0]['values']['z_flag']='#I'
    make_transfer=lambda do |fault|
      a=App.new(fault);n=a.current_network
      n.schema['wn_transfer_node']=n.schema['wn_node'].merge('z_flag'=>'Flag')
      n.data['wn_transfer_node']=[]
      a
    end
    app=make_transfer.call('')
    result=CCTechTypedImport.run(JSON.generate(transfer_plan),source,app,expected,lambda{|*a|true},lambda{false})
    check.call(result['state']=='Committed' && result['created']['wn_transfer_node']==1 && app.current_network.data['wn_transfer_node'].first['z_flag']=='#I','Transfer node and connected pipe commit with verified scalar values and flags')
    # Rows are sorted so nodes come before pipes even if the plan order is reversed.
    ordered=Marshal.load(Marshal.dump(transfer_plan));ordered['rows'].reverse!
    order=CCTechTypedImport.validate_plan!(ordered,source,make_transfer.call(''),expected).map { |r| r['table'] }
    check.call(order.index('wn_transfer_node')<order.index('wn_pipe'),'Ruby places transfer node before dependent pipe even with reversed source order')
    # A pipe endpoint that is not in the plan is rejected.
    missing=Marshal.load(Marshal.dump(transfer_plan));missing['rows'].last['values']['us_node_id']='Missing'
    begin
      CCTechTypedImport.validate_plan!(missing,source,make_transfer.call(''),expected);raise 'Missing endpoint accepted'
    rescue StandardError=>e
      check.call(e.message.include?('Unresolved pipe endpoint'),'Ruby still rejects missing endpoints with transfer nodes')
    end
    # Faults with transfer nodes still restore the empty target.
    ['readback','second-write'].each do |fault|
      app=make_transfer.call(fault)
      result=CCTechTypedImport.run(JSON.generate(transfer_plan),source,app,expected,lambda{|*a|true},lambda{false})
      check.call(result['state']=='RolledBack' && app.current_network.data.values.all?(&:empty?),"Transfer-node #{fault} restores target")
    end
    # The same node_id in two node tables is rejected.
    app=make_transfer.call('')
    bad=Marshal.load(Marshal.dump(transfer_plan));bad['rows'][1]['values']['node_id']='N1'
    begin
      CCTechTypedImport.validate_plan!(bad,source,app,expected);raise 'Duplicate transfer identity accepted'
    rescue StandardError=>e
      check.call(e.message.include?('Duplicate node identity across types'),'Ruby rejects duplicate node identity across transfer and ordinary nodes')
    end
    # A plan field missing from the installed schema blocks before any transaction.
    app=make_transfer.call('')
    bad=Marshal.load(Marshal.dump(transfer_plan));bad['rows'][0]['values']['unknown_field']='populated'
    begin
      CCTechTypedImport.validate_plan!(bad,source,app,expected);raise 'Unknown transfer field accepted'
    rescue StandardError=>e
      check.call(e.message.include?('Field does not exist') && app.current_network.begins==0,'Unknown populated transfer field blocks before transaction')
    end
    # Pipes must not be created before their nodes; a rejected field assignment must
    # name the field in the message and roll everything back.
    app=make_transfer.call('')
    n=app.current_network
    original_new=n.method(:new_row_object)
    n.define_singleton_method(:new_row_object) do |table|
      raise 'Dependent pipe created too early' if table=='wn_pipe' && @data['wn_transfer_node'].empty?
      row=original_new.call(table)
      if table=='wn_transfer_node'
        row.define_singleton_method(:[]=) { |key,value| raise 'Injected transfer assignment rejection' if key=='z'; @values[key]=value }
      end
      row
    end
    result=CCTechTypedImport.run(JSON.generate(transfer_plan),source,app,expected,lambda{|*a|true},lambda{false})
    check.call(result['state']=='RolledBack' && result['message'].include?('wn_transfer_node.z') && n.data.values.all?(&:empty?),'Rejected transfer assignment names the field and rolls back')
    # The WS Pro UI drops an open transaction when GC runs; writes must see GC paused.
    gc_disabled=lambda { was=GC.disable; GC.enable unless was; was }
    ['','write'].each do |fault|
      app=App.new(fault); n=app.current_network; states=[]
      original_new=n.method(:new_row_object)
      n.define_singleton_method(:new_row_object) { |table| states << gc_disabled.call; original_new.call(table) }
      result=CCTechTypedImport.run(JSON.generate(plan),source,app,expected,lambda{|*a|true},lambda{false})
      check.call(!states.empty? && states.all? && !gc_disabled.call && ['Committed','RolledBack'].include?(result['state']),
        "GC stays paused during transaction writes and resumes after #{fault.empty? ? 'commit' : 'rollback'}")
    end
    puts "#{checks} mock transaction checks passed. This does not validate real WS Pro transaction semantics."
  end
end
# Run the checks when this file is loaded (other suites load it for its mocks too).
CCTechImportChecks.run
