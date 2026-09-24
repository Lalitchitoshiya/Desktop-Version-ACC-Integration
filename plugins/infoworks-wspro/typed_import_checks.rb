# Safe mock-only checks: may be run with embedded Ruby, never calls WSApplication.
require 'json'
require 'digest'
require_relative 'typed_import'
module CCTechImportChecks
  Field = Struct.new(:name,:data_type)
  Table = Struct.new(:fields)
  Model = Struct.new(:id,:type)
  Database = Struct.new(:guid)
  class Row
    def initialize(net,table); @net=net; @table=table; @values={}; end
    def []=(key,value); @values[key]=value; end
    def [](key); value=@values[key]; @net.fault=='readback' && key=='x' ? value+1 : value; end
    def write
      raise 'Injected write failure' if @net.fault=='write' || (@net.fault=='second-write' && @net.begins==2)
      @net.data[@table] << self
    end
  end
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
    def transaction_commit; @commits+=1; raise 'Lost commit reply' if @fault=='commit'; end
    def transaction_rollback
      @rollbacks+=1;raise 'Rollback failure' if @fault=='rollback'
      @data.each_value(&:clear)
    end
  end
  class App
    attr_reader :current_network
    def initialize(fault); @current_network=Network.new(fault); end
    def current_database; Database.new('11111111-1111-1111-1111-111111111111'); end
  end
  def self.run
    checks=0
    check=lambda { |ok,name| raise name unless ok; puts "PASS: #{name}"; checks+=1 }
    source='mock source'
    plan={'mappingVersion'=>'wspro-structured-v3','state'=>'PreflightPassed','blockers'=>[],
      'unitsPolicy'=>'Native units and CRS explicitly confirmed for this source and target','sourceSha256'=>Digest::SHA256.hexdigest(source).upcase,
      'rows'=>[
        {'table'=>'wn_node','values'=>{'node_id'=>'N1','x'=>0.0,'y'=>1.0,'z'=>2.0}},
        {'table'=>'wn_node','values'=>{'node_id'=>'N2','x'=>3.0,'y'=>4.0,'z'=>5.0}},
        {'table'=>'wn_pipe','values'=>{'us_node_id'=>'N1','ds_node_id'=>'N2','link_suffix'=>'1','length'=>10.0,'diameter'=>100.0}}
      ]}
    app=App.new('')
    expected=CCTechTargetInspection.identity(app)
    result=CCTechTypedImport.run(JSON.generate(plan),source,app,expected,lambda { |*args| true },lambda {false})
    check.call(result['state']=='Committed' && result['rows']==3 && app.current_network.commits==1,'Mock commit verifies three rows')
    ['write','readback','second-write'].each do |fault|
      app=App.new(fault)
      result=CCTechTypedImport.run(JSON.generate(plan),source,app,expected,lambda { |*args| true },lambda {false})
      check.call(result['state']=='RolledBack' && app.current_network.data.values.all?(&:empty?) && app.current_network.commits==0,"#{fault} restores empty target")
    end
    app=App.new('commit')
    result=CCTechTypedImport.run(JSON.generate(plan),source,app,expected,lambda { |*args| true },lambda {false})
    check.call(result['state']=='OutcomeUnknown' && app.current_network.rollbacks==1,'Uncertain commit is never described as rolled back')
    app=App.new('rollback');ticks=0
    result=CCTechTypedImport.run(JSON.generate(plan),source,app,expected,lambda { |*args| true },lambda {ticks+=1; ticks>3})
    check.call(result['state']=='OutcomeUnknown','Rollback failure remains uncertain')
    app=App.new('');ticks=0
    result=CCTechTypedImport.run(JSON.generate(plan),source,app,expected,lambda { |*args| true },lambda {ticks+=1;ticks>3})
    check.call(result['state']=='RolledBack' && app.current_network.commits==0,'Cancellation before commit rolls back')
    app=App.new('')
    begin
      CCTechTypedImport.run(JSON.generate(plan),source,app,expected,lambda { |*args| false },lambda {false})
      raise 'Denied claim executed'
    rescue StandardError => e
      check.call(e.message=='Durable import claim refused' && app.current_network.begins==0,'Denied claim never starts a transaction')
    end
    app=App.new('')
    begin
      CCTechTypedImport.run(JSON.generate(plan),'tampered',app,expected,lambda { |*args| true },lambda {false})
      raise 'Hash mismatch executed'
    rescue StandardError => e
      check.call(e.message=='Source checksum changed' && app.current_network.begins==0,'Changed source never starts a transaction')
    end
    app=App.new(''); original=Marshal.load(Marshal.dump(plan));original['rows'][0]['values']['x']='invalid'
    begin
      CCTechTypedImport.run(JSON.generate(original),source,app,expected,lambda { |*args| true },lambda {false})
      raise 'Invalid value executed'
    rescue StandardError => e
      check.call(e.message.include?('Invalid numeric syntax') && app.current_network.begins==0,'Invalid field type blocks before claim/write')
    end
    app=App.new('');app.current_network.define_singleton_method(:transaction_rollback) { }
    result=CCTechTypedImport.run(JSON.generate(plan),source,app,expected,lambda { |*args| true },lambda {false})
    check.call(result['state']=='OutcomeUnknown' && app.current_network.commits==0,'No-op rollback cannot reach commit')
    app=App.new('');app.current_network.singleton_class.send(:undef_method,:transaction_rollback)
    begin
      CCTechTypedImport.run(JSON.generate(plan),source,app,expected,lambda { |*args| true },lambda {false})
      raise 'Missing rollback executed'
    rescue StandardError => e
      check.call(e.message.include?('transaction method unavailable') && app.current_network.begins==0,'Missing rollback method blocks before mutation')
    end
    puts "#{checks} mock transaction checks passed. This does not validate real WS Pro transaction semantics."
  end
end
CCTechImportChecks.run
